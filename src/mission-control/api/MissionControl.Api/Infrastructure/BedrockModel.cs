// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Amazon;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Amazon.Runtime;
using Microsoft.Extensions.Options;

namespace MissionControl.Api.Infrastructure;

/// <summary>Bedrock's Converse API, whole and streamed. It takes and returns the Converse types as they are; a test scripts it.</summary>
public interface IBedrockModel
{
    Task<ConverseResponse> Converse(ConverseRequest request, CancellationToken ct);

    /// <summary>The stream's events, in order: MessageStartEvent, ContentBlockStartEvent, ContentBlockDeltaEvent, … MessageStopEvent, ConverseStreamMetadataEvent.</summary>
    IAsyncEnumerable<object> ConverseStream(ConverseStreamRequest request, CancellationToken ct);
}

/// <summary>
/// The real one. Credentials are the two keys under <c>Model:Bedrock</c>, or, when they are empty, whatever AWS's own
/// lookup finds (the AWS_* environment variables, a profile, a role). They never reach the browser.
/// </summary>
public sealed class AwsBedrockModel(IOptions<ModelOptions> options) : IBedrockModel, IDisposable
{
    private readonly Lazy<AmazonBedrockRuntimeClient> _client = new(() => Build(options.Value));

    public Task<ConverseResponse> Converse(ConverseRequest request, CancellationToken ct) => _client.Value.ConverseAsync(request, ct);

    public async IAsyncEnumerable<object> ConverseStream(ConverseStreamRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var response = await _client.Value.ConverseStreamAsync(request, ct);
        var stream = response.Stream;
        // This SDK reads an event stream synchronously, so a worker reads it and hands each event over as it arrives.
        // Leaving early disposes the stream, which ends the worker's read. The client's Timeout is no help there: it
        // covers the wait for the response's headers, not the events after them, so the caller sets the idle limit.
        var events = Channel.CreateUnbounded<object>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        _ = Task.Run(() =>
        {
            try
            {
                foreach (object e in stream)
                    events.Writer.TryWrite(e);
                events.Writer.TryComplete();
            }
            catch (Exception e)
            {
                events.Writer.TryComplete(e);
            }
        }, CancellationToken.None);
        try
        {
            await foreach (var e in events.Reader.ReadAllAsync(ct))
                yield return e;
        }
        finally
        {
            try
            {
                stream.Dispose();
            }
            catch (Exception)
            {
                // The SDK's decoder throws when it is disposed while the worker is still reading; the read has ended all the same.
            }
        }
    }

    private static AmazonBedrockRuntimeClient Build(ModelOptions options)
    {
        var bedrock = options.Bedrock;
        var config = new AmazonBedrockRuntimeConfig
        {
            Timeout = TimeSpan.FromMinutes(options.TimeoutMinutes),
            // One retry policy, not two: Model:Retries asks again and counts each attempt on the call's record,
            // which the SDK's own retries would multiply and hide.
            MaxErrorRetry = 0
        };
        // One or the other: setting the region after the address would put the region's own back.
        if (string.IsNullOrWhiteSpace(bedrock.ServiceUrl))
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(bedrock.Region);
        else
        {
            config.ServiceURL = bedrock.ServiceUrl.Trim();
            config.AuthenticationRegion = bedrock.Region;
        }
        return !string.IsNullOrWhiteSpace(bedrock.AccessKey) && !string.IsNullOrWhiteSpace(bedrock.SecretKey)
            ? new AmazonBedrockRuntimeClient(new BasicAWSCredentials(bedrock.AccessKey.Trim(), bedrock.SecretKey.Trim()), config)
            : new AmazonBedrockRuntimeClient(FallbackCredentialsFactory.GetCredentials(), config);
    }

    public void Dispose()
    {
        if (_client.IsValueCreated)
            _client.Value.Dispose();
    }
}
