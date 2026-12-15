// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Collections.Concurrent;
using System.Net;
using Amazon.BedrockRuntime.Model;
using Amazon.Runtime;
using Microsoft.Extensions.Options;

namespace MissionControl.Api.Infrastructure;

/// <summary>
/// Whether Converse requests carry cache points. They do when <c>Model:Bedrock:PromptCaching</c> is on, until the
/// model refuses one: Bedrock answers a model without prompt caching with a validation error. A request with cache
/// points that is refused that way is made again without them, and when that works the model is called without them
/// from then on, until the API restarts.
/// </summary>
public sealed class BedrockCaching(IOptions<ModelOptions> options)
{
    private readonly ConcurrentDictionary<string, bool> _refused = new();

    public bool Use => options.Value.Bedrock.PromptCaching && !_refused.ContainsKey(options.Value.Bedrock.Model);

    /// <summary>The model took the request once its cache points were left out.</summary>
    public void Refused() => _refused[options.Value.Bedrock.Model] = true;

    /// <summary>Whether Bedrock turned the request itself down, which is how it answers a cache point the model can't take.</summary>
    public static bool MayBeRefusal(Exception e) => e is AmazonServiceException { StatusCode: HttpStatusCode.BadRequest };
}

/// <summary>Which failures are worth another call: the provider was busy or unreachable, not wrong about the request.</summary>
public static class ModelRetry
{
    /// <summary>Bedrock throttled the call, had no capacity, or wasn't ready.</summary>
    public static bool Worth(Exception e) => e is ThrottlingException or ServiceUnavailableException or ModelNotReadyException
        || e is AmazonServiceException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable };

    /// <summary>A model server, or the proxy in front of it, that is down or starting.</summary>
    public static bool Worth(HttpStatusCode status) =>
        status is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
}
