// Copyright 2017 Carnegie Mellon University. All Rights Reserved. See LICENSE.md file for terms.

using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Amazon;
using Amazon.BedrockRuntime;
using Amazon.BedrockRuntime.Model;
using Amazon.Runtime;
using Microsoft.Extensions.Options;

namespace Chronicle.Api.Services;

/// <summary>Bedrock's Converse API, streamed: the words of one reply as they arrive. A test scripts it.</summary>
public interface IBedrockModel
{
    IAsyncEnumerable<string> Write(string system, string task, int maxTokens, CancellationToken ct);
}

/// <summary>
/// The real one. Credentials are the two keys under <c>Model:Bedrock</c>, or, when they are empty, whatever AWS's own
/// lookup finds (the AWS_* environment variables, a profile, a role).
/// </summary>
public sealed class AwsBedrockModel(IOptions<ModelOptions> options) : IBedrockModel, IDisposable
{
    private readonly Lazy<AmazonBedrockRuntimeClient> _client = new(() => Build(options.Value.Bedrock));

    public async IAsyncEnumerable<string> Write(string system, string task, int maxTokens, [EnumeratorCancellation] CancellationToken ct)
    {
        // No sampling settings (temperature, top_p): current Claude models on Bedrock reject them.
        var response = await _client.Value.ConverseStreamAsync(new ConverseStreamRequest
        {
            ModelId = options.Value.Bedrock.Model,
            System = [new SystemContentBlock { Text = system }],
            Messages = [new Message { Role = ConversationRole.User, Content = [new ContentBlock { Text = task }] }],
            InferenceConfig = new InferenceConfiguration { MaxTokens = Math.Max(maxTokens, options.Value.Bedrock.MaxTokens) }
        }, ct);
        using var stream = response.Stream;
        // This SDK reads an event stream synchronously, so a worker reads it and hands each piece over as it arrives.
        // Leaving early disposes the stream, which ends the worker's read.
        var pieces = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        _ = Task.Run(() =>
        {
            try
            {
                foreach (object e in stream)
                    if (e is ContentBlockDeltaEvent { Delta.Text: { Length: > 0 } text })
                        pieces.Writer.TryWrite(text);
                pieces.Writer.TryComplete();
            }
            catch (Exception e)
            {
                pieces.Writer.TryComplete(e);
            }
        }, CancellationToken.None);
        await foreach (var piece in pieces.Reader.ReadAllAsync(ct))
            yield return piece;
    }

    private static AmazonBedrockRuntimeClient Build(BedrockModelOptions bedrock)
    {
        var config = new AmazonBedrockRuntimeConfig
        {
            RegionEndpoint = RegionEndpoint.GetBySystemName(bedrock.Region),
            Timeout = TimeSpan.FromMinutes(5)
        };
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
