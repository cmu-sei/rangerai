// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Collections.Concurrent;
using System.Net;
using Amazon.BedrockRuntime.Model;
using Amazon.Runtime;
using Microsoft.Extensions.Options;

namespace MissionControl.Api.Infrastructure;

/// <summary>
/// Whether Converse requests carry cache points. They do when <c>Model:Bedrock:PromptCaching</c> is on, unless the
/// model has lately refused them: Bedrock answers a model without prompt caching with a validation error. That error
/// has nothing but its message to say what was wrong, so a refused request with cache points is made once more
/// without them, whatever it was refused for. When that works the cache points may have been the trouble, and they
/// are left out for a while: a minute at first, twice as long after each refusal in a row, an hour at most. Then
/// they are tried again, so one request that failed for some other reason doesn't cost the caching for good.
/// </summary>
public sealed class BedrockCaching(IOptions<ModelOptions> options, TimeProvider? clock = null)
{
    /// <summary>How long cache points are left out after the first refusal, and the most they ever are.</summary>
    public static readonly TimeSpan FirstPause = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan MostPause = TimeSpan.FromHours(1);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, (int Refusals, DateTimeOffset Until)> _paused = new();

    public bool Use => options.Value.Bedrock.PromptCaching
        && !(_paused.TryGetValue(options.Value.Bedrock.Model, out var paused) && _clock.GetUtcNow() < paused.Until);

    /// <summary>The model refused a request with cache points and took it without them.</summary>
    public void Refused()
    {
        var now = _clock.GetUtcNow();
        _paused.AddOrUpdate(options.Value.Bedrock.Model, _ => (1, now + FirstPause),
            (_, was) => (was.Refusals + 1, now + TimeSpan.FromTicks(Math.Min(MostPause.Ticks, FirstPause.Ticks << Math.Min(was.Refusals, 10)))));
    }

    /// <summary>The model took a request with its cache points.</summary>
    public void Taken() => _paused.TryRemove(options.Value.Bedrock.Model, out _);

    /// <summary>
    /// Whether Bedrock turned the request itself down, which is how it answers a cache point the model can't take.
    /// The SDK's ValidationException carries no field that says what was invalid, so this can't tell a cache point
    /// from, say, a prompt that is too long.
    /// </summary>
    public static bool MayBeRefusal(Exception e) => e is ValidationException;
}

/// <summary>Which failures are worth another call: the provider was busy or unreachable, not wrong about the request.</summary>
public static class ModelRetry
{
    /// <summary>Bedrock throttled the call, had no capacity, or wasn't ready.</summary>
    public static bool Worth(Exception e) => e is ThrottlingException or ServiceUnavailableException or ModelNotReadyException
        || e is AmazonServiceException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable };

    /// <summary>
    /// A model server, or the proxy in front of it, that is down or starting. Not a 504: the proxy has already waited
    /// its whole timeout for the model, and asking again would wait it out again.
    /// </summary>
    public static bool Worth(HttpStatusCode status) => status is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable;

    /// <summary>
    /// Posts to a local model server, again while it is down, starting or can't be reached, up to
    /// <c>Model:Retries</c> more times. A call that times out is not made again. The answer is whatever came last.
    /// </summary>
    public static async Task<HttpResponseMessage> Send(HttpClient client, Func<HttpRequestMessage> request, HttpCompletionOption read,
        ModelOptions model, ModelCallLog.Pending call, CancellationToken ct)
    {
        for (var retry = 0; ; retry++)
        {
            HttpResponseMessage response;
            try
            {
                using var message = request();
                response = await client.SendAsync(message, read, ct);
            }
            catch (HttpRequestException) when (retry < model.Retries)
            {
                call.Retried();
                await Task.Delay(model.RetryDelay(retry), ct);
                continue;
            }
            if (!Worth(response.StatusCode) || retry >= model.Retries)
                return response;
            response.Dispose();
            call.Retried();
            await Task.Delay(model.RetryDelay(retry), ct);
        }
    }

    /// <summary>Calls Bedrock, again while it is busy, up to <c>Model:Retries</c> more times.</summary>
    public static async Task<T> Call<T>(Func<Task<T>> ask, ModelOptions model, ModelCallLog.Pending call, CancellationToken ct)
    {
        for (var retry = 0; ; retry++)
        {
            try
            {
                return await ask();
            }
            catch (Exception e) when (Worth(e) && retry < model.Retries)
            {
                call.Retried();
                await Task.Delay(model.RetryDelay(retry), ct);
            }
        }
    }
}
